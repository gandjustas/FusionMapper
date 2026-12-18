namespace FusionMapper.Tests;

public class MappingSafetyTests
{
    internal class SequenceSource
    {
        public required IEnumerable<int> Items { get; init; }
    }

    internal sealed class RuntimeSequence : SequenceSource;

    internal sealed class SequenceTarget
    {
        public List<int> Items { get; } = [1, 2, 3];
    }

    [Test]
    public async Task Deferred_view_is_read_before_clearing_its_backing_list()
    {
        var target = new SequenceTarget();
        var original = target.Items;
        var source = new SequenceSource { Items = original.Where(x => x > 1) };

        source.Map().To(target);

        await Assert.That(target.Items).IsSameReferenceAs(original);
        await Assert.That(target.Items.SequenceEqual([2, 3])).IsTrue();

        var runtimeTarget = new SequenceTarget();
        var view = new RuntimeSequence { Items = runtimeTarget.Items.Where(x => x > 1) };
        FusionMapper<RuntimeSequence, SequenceTarget>.Map(view, runtimeTarget);
        await Assert.That(runtimeTarget.Items.SequenceEqual([2, 3])).IsTrue();
    }

    [Test]
    public async Task Deferred_source_can_grow_shrink_and_reuse_the_destination()
    {
        var target = new SequenceTarget();
        var original = target.Items;
        new SequenceSource { Items = Enumerable.Range(0, 1025).Select(i => i * 2) }.Map().To(target);
        await Assert.That(original.SequenceEqual(Enumerable.Range(0, 1025).Select(i => i * 2))).IsTrue();

        new SequenceSource { Items = original }.Map().To(target);
        await Assert.That(original.Count).IsEqualTo(1025);
        new SequenceSource { Items = original.Where(i => i < 0) }.Map().To(target);
        await Assert.That(original.Count).IsEqualTo(0);
        new SequenceSource { Items = new[] { 4, 5 } }.Map().To(target);
        await Assert.That(original.SequenceEqual([4, 5])).IsTrue();
        await Assert.That(target.Items).IsSameReferenceAs(original);
    }

    [Test]
    public async Task Failed_enumeration_preserves_existing_items()
    {
        static IEnumerable<int> Fail()
        {
            yield return 42;
            throw new InvalidOperationException("Enumeration failed");
        }

        var source = new SequenceSource { Items = Fail() };
        var target = new SequenceTarget();
        await Assert.That(() => source.Map().To(target)).Throws<InvalidOperationException>();
        await Assert.That(target.Items.SequenceEqual([1, 2, 3])).IsTrue();
        var runtimeSource = new RuntimeSequence { Items = Fail() };
        await Assert.That(() => FusionMapper<RuntimeSequence, SequenceTarget>.Map(runtimeSource, target))
            .Throws<InvalidOperationException>();
        await Assert.That(target.Items.SequenceEqual([1, 2, 3])).IsTrue();
    }

    internal class Entries
    {
        public Dictionary<string, int> Items { get; } = new(StringComparer.Ordinal) { ["a"] = 1, ["A"] = 2 };
    }

    internal sealed class RuntimeEntries : Entries;

    internal sealed class Destination
    {
        public Dictionary<string, int> Items { get; } = new(StringComparer.OrdinalIgnoreCase) { ["old"] = 3 };
    }

    [Test]
    public async Task Key_collision_preserves_existing_dictionary()
    {
        var target = new Destination();
        await Assert.That(() => new Entries().Map().To(target)).Throws<MappingException>();
        await Assert.That(target.Items.Count).IsEqualTo(1);
        await Assert.That(target.Items["OLD"]).IsEqualTo(3);
    }

    [Test]
    public async Task Runtime_key_collision_preserves_existing_dictionary()
    {
        var target = new Destination();
        await Assert.That(() => FusionMapper<RuntimeEntries, Destination>.Map(new RuntimeEntries(), target))
            .Throws<ArgumentException>();
        await Assert.That(target.Items.Count).IsEqualTo(1);
        await Assert.That(target.Items["OLD"]).IsEqualTo(3);
    }

    internal class Parent
    {
        public int Reads { get; private set; }
        public Child? Child => ++Reads == 1 ? new Child { Id = 7 } : null;
    }

    internal sealed class RuntimeParent : Parent;

    internal sealed class ConcurrentParent : Parent;

    [Test]
    public async Task Concurrent_first_use_preserves_each_callers_values()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            var source = new ConcurrentParent();
            var result = FusionMapper<ConcurrentParent, Flat>.Map(source);
            return (result.ChildId, source.Reads);
        }))).ConfigureAwait(false);

        await Assert.That(results.All(r => r is (7, 1))).IsTrue();
    }

    internal sealed class Child
    {
        public int Id { get; init; }
    }

    internal sealed class Flat
    {
        public int? ChildId { get; set; }
    }

    internal sealed record FlatRecord(int? ChildId);

    [Test]
    public async Task Constructor_arguments_read_nullable_intermediate_once()
    {
        var source = new Parent();
        await Assert.That(source.Map().To<FlatRecord>().ChildId).IsEqualTo(7);
        await Assert.That(source.Reads).IsEqualTo(1);
        await Assert.That(source.Map().To<FlatRecord>().ChildId).IsNull();
    }

    [Test]
    public async Task Flattening_reads_nullable_intermediate_once()
    {
        var source = new Parent();
        await Assert.That(source.Map().To<Flat>().ChildId).IsEqualTo(7);
        await Assert.That(source.Reads).IsEqualTo(1);
        await Assert.That(source.Map().To<Flat>().ChildId).IsNull();
        await Assert.That(new Parent().TryMap().To<Flat>().Value!.ChildId).IsEqualTo(7);
        var target = new Flat();
        new Parent().Map().To(target);
        await Assert.That(target.ChildId).IsEqualTo(7);
    }

    [Test]
    public async Task Runtime_flattening_reads_nullable_intermediate_once()
    {
        var source = new RuntimeParent();
        await Assert.That(FusionMapper<RuntimeParent, Flat>.Map(source).ChildId).IsEqualTo(7);
        await Assert.That(source.Reads).IsEqualTo(1);
        await Assert.That(FusionMapper<RuntimeParent, Flat>.TryMap(new RuntimeParent()).Value!.ChildId).IsEqualTo(7);
        var target = FusionMapper<RuntimeParent, Flat>.Map(new RuntimeParent(), new Flat());
        await Assert.That(target.ChildId).IsEqualTo(7);
    }
}
