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

Install [FusionMapper.Testing](https://www.nuget.org/packages/FusionMapper.Testing) and use
`AllocationGate` to pin per-call allocations against a hand-written baseline:

```bash
dotnet add package FusionMapper.Testing
```

```csharp
using FusionMapper.Testing;

var mapped = AllocationGate.MeasureBytes(() => source.Map().To<Dto>(), 1000);
var handWritten = AllocationGate.MeasureBytes(() => new Dto { Name = source.Name }, 1000);
await Assert.That(mapped).IsEqualTo(handWritten);
```

See [performance.md](performance.md) for the CI gates and the AOT smoke.

## Mapping coverage (runtime fallback)

On .NET 9+ with interceptors, unmapped members are compile-time diagnostics (FMAP005). In runtime
fallback mode (.NET 8 or `EnableFusionMapperInterceptor=false`) pairs the generator could not produce
are built at runtime — `MappingCoverage` from FusionMapper.Testing is the test-time safety net:

```csharp
using FusionMapper.Testing;

// Throws MappingCoverageException listing every target member with no matching source member.
MappingCoverage.AssertAllMembersMapped<Order, OrderDto>();

// Or inspect the list:
IReadOnlyList<string> unmapped = MappingCoverage.GetUnmappedMembers<Order, OrderDto>();
```

It mirrors the name conventions (exact, case-insensitive, leading underscores, flattening,
collection aggregates such as `ItemsCount` / `ItemsValueSum` / `ItemsNameFirstOrDefault`) and
honors `[FusionMapperIgnore]` / `[FusionMapperProperty]`. It is a name-based approximation: type
compatibility stays with the compile-time diagnostics and the runtime mapper.

## Both runtime modes

CI runs the suite twice: with interceptors (the generated path) and with
`-p:EnableFusionMapperInterceptor=false` (pre-registration + runtime fallback). If your library
supports .NET 8 consumers, run your mapping tests in both modes too.
