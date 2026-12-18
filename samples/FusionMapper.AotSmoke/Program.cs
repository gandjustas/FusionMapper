using FusionMapper;
using FusionMapper.AotSmoke;
using FusionMapper.Testing;

// NativeAOT/trim smoke: the interceptor-owned mapping path must publish without
// trim/AOT warnings and keep the same allocation budgets inside the native binary.
// The runtime expression fallback is intentionally not exercised here.

const int iterations = 1000;

var person = new PersonSource { Name = "Ada", Age = 36 };

var mapped = person.Map().To<PersonTarget>();
if (mapped.Name != "Ada" || mapped.Age != 36)
{
    throw new InvalidOperationException("Flat mapping produced wrong values under AOT.");
}

var flat = AllocationGate.MeasureBytes(() => person.Map().To<PersonTarget>(), iterations);
var flatHandWritten = AllocationGate.MeasureBytes(
    () => new PersonTarget { Name = person.Name, Age = person.Age }, iterations);
if (flatHandWritten == 0)
{
    throw new InvalidOperationException("Flat baseline allocated 0 B — the measurement is invalid.");
}

Check("flat map", flat, flatHandWritten);

var tryResult = person.TryMap().To<PersonTarget>();
if (!tryResult.IsSuccess || tryResult.Value!.Name != "Ada" || tryResult.Value.Age != 36)
{
    throw new InvalidOperationException("TryMap produced wrong values under AOT.");
}

var tryFlat = AllocationGate.MeasureBytes(() => person.TryMap().To<PersonTarget>().Value, iterations);
Check("TryMap flat", tryFlat, flatHandWritten);

var existing = new PersonTarget();
var update = AllocationGate.MeasureBytes(() => person.Map().To(existing), iterations);
Check("update-in-place", update, 0);

var order = new OrderSource
{
    Id = 42,
    Lines = [.. Enumerable.Range(0, 16).Select(static i => new LineSource { Sku = "sku", Amount = i })],
};

var orderMapped = order.Map().To<OrderTarget>();
if (orderMapped.Id != 42 || orderMapped.Lines.Count != 16 || orderMapped.Lines[3].Amount != 3)
{
    throw new InvalidOperationException("Nested collection mapping produced wrong values under AOT.");
}

var nested = AllocationGate.MeasureBytes(() => order.Map().To<OrderTarget>(), iterations);
var nestedHandWritten = AllocationGate.MeasureBytes(
    () => new OrderTarget
    {
        Id = order.Id,
        Lines = MapLines(order.Lines),
    },
    iterations);
Check("nested + list map", nested, nestedHandWritten);

var orderExisting = new OrderTarget();
var orderUpdate = AllocationGate.MeasureBytes(() => order.Map().To(orderExisting), iterations);
var orderUpdateHandWritten = AllocationGate.MeasureBytes(
    () =>
    {
        var lines = MapLines(order.Lines);
        orderExisting.Id = order.Id;
        orderExisting.Lines.Clear();
        orderExisting.Lines.AddRange(lines);
        return orderExisting;
    },
    iterations);
Check("update-in-place with collection", orderUpdate, orderUpdateHandWritten);

var destination = new SnapshotTarget();
var snapshot = new SnapshotSource { Items = destination.Items.Where(i => i > 1) };
snapshot.Map().To(destination);
if (!destination.Items.SequenceEqual([2, 3]) || destination.CustomerAge != 36 || snapshot.Reads != 1)
{
    throw new InvalidOperationException("Deferred list or nullable path failed under AOT.");
}

snapshot.Entries.Add("a", 1);
snapshot.Entries.Add("A", 2);
try
{
    snapshot.Map().To(destination);
    throw new InvalidOperationException("Expected a key collision under AOT.");
}
catch (MappingException ex) when (ex.InnerException is ArgumentException)
{
    if (destination.Entries.Count != 1 || destination.Entries["OLD"] != 3)
    {
        throw new InvalidOperationException("Key collision corrupted the destination under AOT.", ex);
    }
}

Console.WriteLine("AOT smoke: all allocation budgets and mutation checks hold.");

static void Check(string label, long actual, long budget)
{
    if (actual > budget)
    {
        throw new InvalidOperationException(
            $"{label}: allocated {actual} B over {iterations} calls, budget {budget} B.");
    }

    Console.WriteLine($"{label}: {actual} B <= {budget} B — OK");
}

static List<LineTarget> MapLines(List<LineSource> lines)
{
    var destination = new List<LineTarget>(lines.Count);
    foreach (var line in lines)
    {
        destination.Add(new LineTarget { Sku = line.Sku, Amount = line.Amount });
    }

    return destination;
}

namespace FusionMapper.AotSmoke
{
    public sealed class SnapshotSource
    {
        public required IEnumerable<int> Items { get; init; }
        public int Reads { get; private set; }
        public PersonSource? Customer => ++Reads == 1 ? new PersonSource { Age = 36 } : null;
        public Dictionary<string, int> Entries { get; } = new(StringComparer.Ordinal) { ["old"] = 3 };
    }

    public sealed class SnapshotTarget
    {
        public List<int> Items { get; } = [1, 2, 3];
        public int? CustomerAge { get; set; }
        public Dictionary<string, int> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class PersonSource
    {
        public string Name { get; set; } = string.Empty;
        public int Age { get; set; }
    }

    public sealed class PersonTarget
    {
        public string Name { get; set; } = string.Empty;
        public int Age { get; set; }
    }

    public sealed class LineSource
    {
        public string Sku { get; set; } = string.Empty;
        public decimal Amount { get; set; }
    }

    public sealed class LineTarget
    {
        public string Sku { get; set; } = string.Empty;
        public decimal Amount { get; set; }
    }

    public sealed class OrderSource
    {
        public int Id { get; set; }
        public List<LineSource> Lines { get; set; } = [];
    }

    public sealed class OrderTarget
    {
        public int Id { get; set; }
        public List<LineTarget> Lines { get; set; } = [];
    }
}
