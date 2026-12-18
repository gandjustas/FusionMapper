# Mapping conventions

FusionMapper is zero-configuration: members are matched by name at compile time. There is no
fluent configuration API — the conventions below are the contract, with two opt-in attribute
escape hatches: [`[FusionMapperProperty]`](#explicit-source-paths) for explicit source paths and
[`[FusionMapperConversion]`](#user-defined-conversions) for user-defined conversions.

## Member matching

Properties and fields are matched by:

1. **Exact name** — `Name` → `Name`.
2. **Case-insensitive** — `nAmE` → `Name`.
3. **Leading underscores** — `_name` → `Name`.
4. **Flattening** — concatenated nested paths: `Customer.Address.City` → `CustomerAddressCity`.

Exact matches win over case-insensitive ones. Target members with no match keep their default values
and produce [FMAP005](diagnostics.md#fmap005--unmapped-target-members); mark intentionally unmapped
members with `[FusionMapperIgnore]`.

## Explicit source paths

`[FusionMapperProperty("path")]` on a target property or field overrides name matching with an
explicit source path. Dotted paths walk nested members; segments match exact, then case-insensitive.

```csharp
public class UserDto
{
    [FusionMapperProperty("FullName")]                 // rename
    public string Name { get; set; }

    [FusionMapperProperty("Customer.Address.City")]    // nested path
    public string? City { get; set; }
}
```

- The attribute also applies to the matching constructor parameter (positional records:
  `record UserDto([property: FusionMapperProperty("FullName")] string Name)`).
- Nullable intermediates get the same safe null checks as convention-based flattening.
- An unresolvable path is a compile-time error ([FMAP011](diagnostics.md#fmap011--explicit-source-path-cannot-be-resolved)),
  not a silent fallback. Combine with `[FusionMapperIgnore]` to leave the member intentionally unmapped.

## Nullability

NRT annotations are analyzed at compile time:

- Nullable intermediates in flattened paths get safe null checks.
- `null` source → `null`/default target for reference and nullable targets.
- Nullable → non-nullable assignment fails fast instead of silently producing `null`.

## Constructors

The best constructor is selected automatically (most mapped parameters wins). `required` and `init`
members are supported; unfillable ones produce [FMAP009](diagnostics.md#fmap009--no-suitable-constructor--required-members).

## Conversions

- Implicit and explicit casts.
- enum ↔ string, enum ↔ int.
- `Nullable<T>` wrapping/unwrapping.

## User-defined conversions

A static method marked with `[FusionMapperConversion]` becomes the mapping for the pair
(parameter type → return type). It wins over all conventions — including same-type assignment —
and applies everywhere the pair appears: top-level calls, nested members, collection elements,
dictionary keys/values.

```csharp
public static class Conversions
{
    [FusionMapperConversion]
    public static Money Map(decimal amount) => new Money(amount);
}

// Anywhere a decimal → Money mapping is needed, the generator calls Conversions.Map:
var dto = order.Map().To<OrderDto>();   // OrderDto.Total is Money, Order.Total is decimal
```

Rules:

- The method must be static, non-generic, public or internal, in a non-generic type, in the same
  assembly, with exactly one parameter.
- The generator calls the method as-is and never analyzes its body — a user conversion therefore
  **breaks recursive/cyclic graphs** (FMAP007) for the pairs it covers.
- Null sources follow the library convention: `null` → `default`, the conversion is not invoked.
- Exceptions thrown by the conversion surface through `TryMap` as `mapping.failed`
  (with an indexed/keyed path inside collections and dictionaries).
- User conversions cannot be translated to SQL: using them in `Project().To<T>()` is a
  compile-time error (FMAP001).
- If several methods cover the same pair, the lexicographically first full name wins (deterministic).

## Collections

Arrays, `List<T>`, `IEnumerable<T>`/`IList<T>`/`IReadOnlyList<T>`/`ICollection<T>`, and custom
collections (via `IEnumerable<T>` constructor, `AddRange`, or `Add`). The generator picks the cheapest
materialization at compile time:

- Same-type elements → bulk copy / constructor injection.
- Element conversion → pre-sized loops (`MapList`/`MapCollection`), no LINQ iterators on the hot path.
- Collection expressions for array spreads.
- Unknown-size sources (iterators, `Where` chains) → `Enumerable.ToArray`: measured faster and
  leaner than manual buffers on .NET 10/11; on .NET 8 the picture is mixed (Iterator sources favor
  pooled buffers, `Where` favors LINQ) — see `UnknownSizeCollectionBenchmark`, run per TFM.
  Trade-off: on the `Map` path element error paths (`[i]`) are only produced for sources with a
  known size. [`TryMap`](trymap.md) always produces them, using a pooled buffer for unknown-size
  sources — the fast `Map` path is left untouched.

Mapping into an existing object **clears and refills** the collection in place, preserving the
reference. The mapper reads the input before clearing the destination, so even a deferred
sequence over the destination can be used as the source. Element failures are wrapped
with a full path (`Items[3].Color`) — see [TryMap](trymap.md).

## Dictionaries

`Dictionary<K,V>`, `IDictionary<K,V>`, `IReadOnlyDictionary<K,V>` and custom dictionary types are
mapped key-wise and value-wise with the same conventions (including user-defined conversions):

```csharp
var dto = entity.Map().To<OrderDto>();   // Dictionary<string, Line> → Dictionary<string, LineDto>
```

- Interface targets are materialized as `Dictionary<K,V>`; concrete targets (e.g. `SortedDictionary<K,V>`)
  need a public parameterless constructor and a public `Add(key, value)`.
- When the source has `Count` and the target is `Dictionary<K,V>`, capacity is pre-allocated.
- In-place updates stage the entries before clearing the destination. For a standard
  `Dictionary<K,V>`, staging uses the destination comparer. If two converted keys collide,
  the original entries survive. Custom dictionaries may still throw during insertion.
- Element failures are wrapped with a keyed path (`Items[bad].City`) — see [TryMap](trymap.md).
- Dictionary mapping cannot be translated to SQL: `Project().To<T>()` with dictionaries is a
  compile-time error (FMAP001).
- Same-type pairs (`Dictionary<K,V>` → `Dictionary<K,V>`) follow the general same-type rule:
  the source reference is returned as-is, no copy is made.

## Aggregates

By target naming convention: `Count`, `Any`, `All`, `Sum`, `Average`, `Max`, `Min`, `First`, `Last`,
`FirstOrDefault`, `LastOrDefault`.

```csharp
public class OrderDto
{
    public int LinesCount { get; set; }                  // Lines.Count()
    public bool LinesIsActiveAny { get; set; }           // Lines.Any(x => x.IsActive)
    public decimal LinesAmountSum { get; set; }          // Lines.Sum(x => x.Amount)
    public string? LinesNameFirstOrDefault { get; set; } // Lines.Select(x => x.Name).FirstOrDefault()
}
```

## Mapping into an existing object

```csharp
source.Map().To(existingDto);
```

Settable members are assigned; nested objects, collections and dictionaries are mutated in place.
`init`-only members are left untouched. Returns the same target instance.

## Startup validation (runtime fallback)

In runtime-fallback mode (.NET 8 or `EnableFusionMapperInterceptor=false`) pairs the generator could
not produce are compiled by the runtime builder **on first call** — a bad pair fails in production,
not at startup. Opt-in eager validation moves that failure to module initialization:

```xml
<PropertyGroup>
  <FusionMapperValidateAtStartup>true</FusionMapperValidateAtStartup>
</PropertyGroup>
```

The generator emits a `ModuleInitializer` that forces compilation of every discovered pair it could
not generate and throws a single `AggregateException` listing all failures (with the pair and call
kind in each inner message). Pairs with generated mappers are already compiled and are not re-checked.
The option has no effect when interceptors are active — there, failed pairs are compile-time errors.

Limitation: the runtime builder embeds some failures as throw-expressions inside the compiled
delegate (e.g. mapping into an instance with no writable members); those still surface on invocation,
not at startup.

The same compilation can be forced manually — useful for warm-up in tests or benchmarks:

```csharp
FusionMapper<Order, OrderDto>.EnsureMapCompiled();      // creation delegate
FusionMapper<Order, OrderDto>.EnsureAssignerCompiled(); // existing-instance delegate
FusionMapper<Order, OrderDto>.EnsureTryMapCompiled();   // path-aware TryMap delegate
FusionMapper<Order, OrderDto>.EnsureProjectorCompiled();// projection expression
```

## Not supported (by design)

Fluent runtime configuration (profiles, `CreateMap`), cyclic/recursive graphs without a user-defined
conversion to break the cycle, runtime polymorphism, anonymous types.
