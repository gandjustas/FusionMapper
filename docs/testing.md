# Testing mappings

FusionMapper mappings are plain static calls — test them like any other code, no DI or configuration
setup required.

## Unit-testing a mapping

```csharp
[Test]
public async Task Maps_order_to_dto()
{
    var order = new Order { Id = 42, Customer = new Customer { Name = "Ada" } };

    var dto = order.Map().To<OrderDto>();

    await Assert.That(dto.Id).IsEqualTo(42);
    await Assert.That(dto.CustomerName).IsEqualTo("Ada");
}
```

The repository uses TUnit; any test framework works.

## Testing failure paths

- **Compile-time failures** (incompatible types, recursion, unfillable constructors) are diagnostics —
  assert them with generator tests (`tests/FusionMapper.SourceGenerator.Tests`) or rely on
  warnings-as-errors in your own build.
- **Runtime failures** — use `TryMap` and assert on `MappingResult`:

```csharp
var result = request.TryMap().To<User>();
await Assert.That(result.IsSuccess).IsFalse();
await Assert.That(result.Error!.Code).IsEqualTo("mapping.failed");
```

## Allocation regression tests

Use `AllocationGate` (linked from `tests/FusionMapper.Tests/AllocationGate.cs`) to pin per-call
allocations against a hand-written baseline:

```csharp
var mapped = AllocationGate.MeasureBytes(() => source.Map().To<Dto>(), 1000);
var handWritten = AllocationGate.MeasureBytes(() => new Dto { Name = source.Name }, 1000);
await Assert.That(mapped).IsEqualTo(handWritten);
```

See [performance.md](performance.md) for the CI gates and the AOT smoke.

## Both runtime modes

CI runs the suite twice: with interceptors (the generated path) and with
`-p:EnableFusionMapperInterceptor=false` (pre-registration + runtime fallback). If your library
supports .NET 8 consumers, run your mapping tests in both modes too.
