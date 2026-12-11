# FusionMapper.Testing

Testing helpers for [FusionMapper](https://www.nuget.org/packages/FusionMapper):

- **`AllocationGate`** — precise per-call allocation measurement (`GC.GetAllocatedBytesForCurrentThread`)
  for allocation regression gates: warm-up absorbs JIT/static-initialization costs, a static sink
  defeats escape analysis, and the measured delta contains only what the mapping allocates.
- **`MappingCoverage`** — reflection-based check that every writable target member has a matching
  source member (exact, case-insensitive, leading-underscore, flattened paths; honors
  `[FusionMapperIgnore]` and `[FusionMapperProperty]`). A safety net for the runtime fallback path
  (.NET 8 or interceptors disabled), where some pairs are built at runtime instead of compile time.

```csharp
using FusionMapper.Testing;

// Allocation gate: the mapper must not allocate more than a hand-written mapping.
var mapped = AllocationGate.MeasureBytes(() => source.Map().To<Dto>(), 1000);
var handWritten = AllocationGate.MeasureBytes(() => new Dto { Name = source.Name }, 1000);
Assert.Equal(handWritten, mapped);

// Coverage gate: no target member silently keeps its default value.
MappingCoverage.AssertAllMembersMapped<Order, OrderDto>();
```

See the [testing guide](https://github.com/gandjustas/FusionMapper/blob/main/docs/testing.md).